ALTER TABLE document_content_item_versions
    ADD CONSTRAINT uq_document_content_item_versions_tenant_item_version
        UNIQUE (tenant_id, item_version_id);

CREATE TABLE document_content_thumbnail_artifacts (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    item_version_id uuid NOT NULL,
    profile text NOT NULL CHECK (length(btrim(profile)) BETWEEN 1 AND 128),
    artifact_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, item_version_id, profile),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id),
    FOREIGN KEY (tenant_id, item_version_id)
        REFERENCES document_content_item_versions(tenant_id, item_version_id),
    FOREIGN KEY (tenant_id, artifact_id)
        REFERENCES document_artifacts(tenant_id, artifact_id),
    UNIQUE (tenant_id, artifact_id)
);

CREATE INDEX ix_content_thumbnail_artifacts_document
    ON document_content_thumbnail_artifacts(tenant_id, document_id, item_version_id);

COMMENT ON TABLE document_content_thumbnail_artifacts IS
    'Encrypted derived thumbnails keyed by immutable content-item revision and renderer profile.';
