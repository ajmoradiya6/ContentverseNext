ALTER TABLE rooms
    ADD CONSTRAINT uq_rooms_tenant_room UNIQUE (tenant_id, room_id);

ALTER TABLE documents
    ALTER COLUMN current_version_object_key DROP NOT NULL,
    ADD COLUMN room_id uuid NULL,
    ADD COLUMN current_version_id uuid NULL,
    ADD COLUMN status text NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'Deleted', 'Migrating', 'Quarantined')),
    ADD COLUMN created_by text NULL,
    ADD COLUMN row_version bigint NOT NULL DEFAULT 1,
    ADD CONSTRAINT fk_documents_room
        FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
    ADD CONSTRAINT uq_documents_tenant_document UNIQUE (tenant_id, document_id);

COMMENT ON COLUMN documents.current_version_object_key IS
    'Deprecated compatibility column. New content is represented by document_versions and document_artifacts.';

CREATE TABLE storage_locations (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    storage_id text NOT NULL,
    display_name text NOT NULL,
    provider_type text NOT NULL CHECK (provider_type IN ('Filesystem', 'S3')),
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'ReadOnly', 'Disabled')),
    is_default boolean NOT NULL DEFAULT false,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, storage_id)
);

CREATE UNIQUE INDEX uq_storage_locations_default
    ON storage_locations(tenant_id) WHERE is_default;

CREATE TABLE document_versions (
    version_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_number integer NOT NULL CHECK (version_number > 0),
    revision_number integer NOT NULL DEFAULT 0 CHECK (revision_number >= 0),
    state text NOT NULL CHECK (state IN ('Committed', 'Superseded', 'Quarantined')),
    comment text NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id),
    UNIQUE (tenant_id, document_id, version_number, revision_number),
    UNIQUE (tenant_id, version_id)
);

ALTER TABLE documents
    ADD CONSTRAINT fk_documents_current_version
        FOREIGN KEY (tenant_id, current_version_id)
        REFERENCES document_versions(tenant_id, version_id)
        DEFERRABLE INITIALLY DEFERRED;

CREATE TABLE storage_objects (
    object_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    storage_id text NOT NULL,
    object_key text NOT NULL,
    plaintext_size_bytes bigint NOT NULL CHECK (plaintext_size_bytes >= 0),
    ciphertext_size_bytes bigint NOT NULL CHECK (ciphertext_size_bytes >= 0),
    plaintext_sha256 text NOT NULL CHECK (plaintext_sha256 ~ '^[0-9a-f]{64}$'),
    encryption_algorithm text NOT NULL CHECK (encryption_algorithm = 'AES-256-GCM-CHUNKED'),
    encryption_key_id text NOT NULL,
    encryption_chunk_size integer NOT NULL CHECK (encryption_chunk_size BETWEEN 65536 AND 16777216),
    status text NOT NULL CHECK (status IN ('Available', 'Deleting', 'Deleted', 'Quarantined')),
    created_at timestamptz NOT NULL DEFAULT now(),
    deleted_at timestamptz NULL,
    FOREIGN KEY (tenant_id, storage_id)
        REFERENCES storage_locations(tenant_id, storage_id),
    UNIQUE (tenant_id, storage_id, object_key),
    UNIQUE (tenant_id, object_id)
);

CREATE TABLE document_artifacts (
    artifact_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    object_id uuid NOT NULL,
    artifact_type text NOT NULL CHECK (artifact_type IN (
        'Original', 'Page', 'Thumbnail', 'Annotation', 'Preview', 'ExtractedText',
        'Redaction', 'Signature', 'PageMetadata', 'Other')),
    page_number integer NULL CHECK (page_number IS NULL OR page_number > 0),
    ordinal integer NOT NULL DEFAULT 0 CHECK (ordinal >= 0),
    generation integer NOT NULL DEFAULT 1 CHECK (generation > 0),
    original_file_name text NOT NULL,
    media_type text NOT NULL,
    supersedes_artifact_id uuid NULL REFERENCES document_artifacts(artifact_id),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id),
    FOREIGN KEY (tenant_id, version_id)
        REFERENCES document_versions(tenant_id, version_id),
    FOREIGN KEY (tenant_id, object_id)
        REFERENCES storage_objects(tenant_id, object_id),
    UNIQUE (version_id, artifact_type, page_number, ordinal, generation)
);

CREATE INDEX ix_document_versions_manifest
    ON document_versions(tenant_id, document_id, version_number DESC, revision_number DESC);
CREATE INDEX ix_document_artifacts_manifest
    ON document_artifacts(tenant_id, version_id, artifact_type, page_number, ordinal);
CREATE INDEX ix_storage_objects_tenant_status
    ON storage_objects(tenant_id, status, created_at);
