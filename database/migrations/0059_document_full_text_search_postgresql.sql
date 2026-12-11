CREATE TABLE document_full_text_pages (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    room_id uuid NOT NULL,
    page_number integer NOT NULL CHECK (page_number > 0),
    content_text text NOT NULL,
    search_vector tsvector GENERATED ALWAYS AS (to_tsvector('simple', content_text)) STORED,
    indexed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, document_id, version_id, page_number),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, version_id)
        REFERENCES document_versions(tenant_id, version_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id)
        REFERENCES rooms(tenant_id, room_id)
);

CREATE INDEX ix_document_full_text_pages_search
    ON document_full_text_pages USING gin (search_vector);
CREATE INDEX ix_document_full_text_pages_scope
    ON document_full_text_pages (tenant_id, room_id, document_id, version_id);

COMMENT ON TABLE document_full_text_pages IS
    'Permission-scoped OCR text for document versions whose immutable Capture policy enables repository full-text search.';
