CREATE TABLE document_content_items (
    content_item_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal >= 0),
    current_item_version_id uuid NULL,
    status text NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'Archived', 'Deleted', 'Quarantined')),
    created_by text NOT NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id),
    UNIQUE (tenant_id, document_id, content_item_id),
    UNIQUE (tenant_id, document_id, ordinal)
);

CREATE TABLE document_content_item_versions (
    item_version_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    content_item_id uuid NOT NULL,
    document_version_id uuid NOT NULL,
    artifact_id uuid NOT NULL REFERENCES document_artifacts(artifact_id),
    version_number integer NOT NULL CHECK (version_number > 0),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 512),
    media_type text NOT NULL,
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    plaintext_sha256 text NOT NULL CHECK (plaintext_sha256 ~ '^[0-9a-f]{64}$'),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id, content_item_id)
        REFERENCES document_content_items(tenant_id, document_id, content_item_id),
    FOREIGN KEY (tenant_id, document_version_id)
        REFERENCES document_versions(tenant_id, version_id),
    UNIQUE (tenant_id, content_item_id, item_version_id),
    UNIQUE (tenant_id, content_item_id, version_number)
);

ALTER TABLE document_content_items
    ADD CONSTRAINT fk_document_content_items_current_version
        FOREIGN KEY (tenant_id, content_item_id, current_item_version_id)
        REFERENCES document_content_item_versions(tenant_id, content_item_id, item_version_id)
        DEFERRABLE INITIALLY DEFERRED;

CREATE TABLE document_revision_content_items (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    document_version_id uuid NOT NULL,
    content_item_id uuid NOT NULL,
    item_version_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal >= 0),
    PRIMARY KEY (tenant_id, document_version_id, content_item_id),
    FOREIGN KEY (tenant_id, document_version_id)
        REFERENCES document_versions(tenant_id, version_id),
    FOREIGN KEY (tenant_id, document_id, content_item_id)
        REFERENCES document_content_items(tenant_id, document_id, content_item_id),
    FOREIGN KEY (tenant_id, content_item_id, item_version_id)
        REFERENCES document_content_item_versions(tenant_id, content_item_id, item_version_id)
);

CREATE INDEX ix_document_content_items_navigation
    ON document_content_items(tenant_id, document_id, status, ordinal, content_item_id);

CREATE INDEX ix_document_content_item_versions_history
    ON document_content_item_versions(tenant_id, content_item_id, version_number DESC);

CREATE INDEX ix_document_revision_content_items_manifest
    ON document_revision_content_items(tenant_id, document_id, document_version_id, ordinal);

WITH original_artifacts AS (
    SELECT
        a.tenant_id,
        a.document_id,
        a.version_id,
        a.artifact_id,
        a.original_file_name,
        a.media_type,
        o.plaintext_size_bytes,
        o.plaintext_sha256,
        row_number() OVER (
            PARTITION BY a.tenant_id, a.document_id, a.version_id
            ORDER BY a.ordinal, a.generation DESC, a.artifact_id
        ) AS artifact_rank
    FROM document_artifacts a
    JOIN storage_objects o
      ON o.tenant_id = a.tenant_id
     AND o.object_id = a.object_id
    WHERE a.artifact_type = 'Original'
      AND o.status = 'Available'
)
INSERT INTO document_content_items (
    content_item_id, tenant_id, document_id, ordinal, status,
    created_by, created_at, updated_at
)
SELECT
    md5(d.tenant_id || ':' || d.document_id::text)::uuid,
    d.tenant_id,
    d.document_id,
    0,
    CASE WHEN d.status = 'Archived' THEN 'Archived' ELSE 'Active' END,
    COALESCE(v.created_by, 'migration'),
    d.created_at,
    d.updated_at
FROM documents d
LEFT JOIN document_versions v
  ON v.tenant_id = d.tenant_id
 AND v.version_id = d.current_version_id
WHERE EXISTS (
    SELECT 1
    FROM original_artifacts oa
    WHERE oa.tenant_id = d.tenant_id
      AND oa.document_id = d.document_id
      AND oa.artifact_rank = 1
);

WITH original_artifacts AS (
    SELECT
        a.tenant_id,
        a.document_id,
        a.version_id,
        a.artifact_id,
        a.original_file_name,
        a.media_type,
        o.plaintext_size_bytes,
        o.plaintext_sha256,
        row_number() OVER (
            PARTITION BY a.tenant_id, a.document_id, a.version_id
            ORDER BY a.ordinal, a.generation DESC, a.artifact_id
        ) AS artifact_rank
    FROM document_artifacts a
    JOIN storage_objects o
      ON o.tenant_id = a.tenant_id
     AND o.object_id = a.object_id
    WHERE a.artifact_type = 'Original'
      AND o.status = 'Available'
)
INSERT INTO document_content_item_versions (
    item_version_id, tenant_id, document_id, content_item_id,
    document_version_id, artifact_id, version_number, name, media_type,
    size_bytes, plaintext_sha256, created_by, created_at
)
SELECT
    md5(v.tenant_id || ':' || v.version_id::text)::uuid,
    v.tenant_id,
    v.document_id,
    md5(v.tenant_id || ':' || v.document_id::text)::uuid,
    v.version_id,
    oa.artifact_id,
    row_number() OVER (
        PARTITION BY v.tenant_id, v.document_id
        ORDER BY v.version_number, v.revision_number, v.created_at, v.version_id
    ),
    oa.original_file_name,
    oa.media_type,
    oa.plaintext_size_bytes,
    oa.plaintext_sha256,
    v.created_by,
    v.created_at
FROM document_versions v
JOIN original_artifacts oa
  ON oa.tenant_id = v.tenant_id
 AND oa.document_id = v.document_id
 AND oa.version_id = v.version_id
 AND oa.artifact_rank = 1;

UPDATE document_content_items ci
SET current_item_version_id = civ.item_version_id
FROM documents d
JOIN document_content_item_versions civ
  ON civ.tenant_id = d.tenant_id
 AND civ.document_id = d.document_id
 AND civ.document_version_id = d.current_version_id
WHERE ci.tenant_id = d.tenant_id
  AND ci.document_id = d.document_id;

INSERT INTO document_revision_content_items (
    tenant_id, document_id, document_version_id,
    content_item_id, item_version_id, ordinal
)
SELECT
    civ.tenant_id,
    civ.document_id,
    civ.document_version_id,
    civ.content_item_id,
    civ.item_version_id,
    ci.ordinal
FROM document_content_item_versions civ
JOIN document_content_items ci
  ON ci.tenant_id = civ.tenant_id
 AND ci.document_id = civ.document_id
 AND ci.content_item_id = civ.content_item_id;

COMMENT ON TABLE document_content_items IS
    'Ordered logical files that make up one compound document. Content items are independently addressable and versioned.';
COMMENT ON TABLE document_revision_content_items IS
    'Immutable snapshot of the content-item versions visible in each document revision.';
