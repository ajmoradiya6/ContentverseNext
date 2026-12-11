CREATE TABLE document_semantic_indexes (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    room_id uuid NOT NULL,
    status text NOT NULL CHECK (status IN ('Queued', 'Processing', 'Ready', 'Failed')),
    embedding_model_id text NOT NULL,
    embedding_dimensions integer NULL CHECK (embedding_dimensions BETWEEN 1 AND 4096),
    chunk_count integer NOT NULL DEFAULT 0 CHECK (chunk_count >= 0),
    error_code text NULL,
    error_message text NULL,
    indexed_at timestamptz NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, document_id, version_id),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, version_id) REFERENCES document_versions(tenant_id, version_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id)
);

CREATE TABLE document_semantic_chunks (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    chunk_id uuid NOT NULL,
    page_number integer NOT NULL CHECK (page_number > 0),
    chunk_ordinal integer NOT NULL CHECK (chunk_ordinal > 0),
    content_text text NOT NULL CHECK (length(content_text) BETWEEN 1 AND 8000),
    embedding real[] NOT NULL CHECK (cardinality(embedding) BETWEEN 1 AND 4096),
    PRIMARY KEY (tenant_id, document_id, version_id, chunk_id),
    UNIQUE (tenant_id, document_id, version_id, page_number, chunk_ordinal),
    FOREIGN KEY (tenant_id, document_id, version_id)
        REFERENCES document_semantic_indexes(tenant_id, document_id, version_id) ON DELETE CASCADE
);

CREATE INDEX ix_document_semantic_chunks_page
    ON document_semantic_chunks(tenant_id, document_id, version_id, page_number);

CREATE TABLE document_ai_answers (
    job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    question text NOT NULL CHECK (length(question) BETWEEN 1 AND 2000),
    model_id text NOT NULL,
    answer_json jsonb NOT NULL,
    completed_at timestamptz NOT NULL,
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, version_id) REFERENCES document_versions(tenant_id, version_id) ON DELETE CASCADE
);

CREATE INDEX ix_document_ai_answers_document
    ON document_ai_answers(tenant_id, document_id, version_id, completed_at DESC);

COMMENT ON TABLE document_semantic_chunks IS
    'Version-scoped OCR text chunks and portable float-array embeddings used for permission-checked document retrieval.';
COMMENT ON TABLE document_ai_answers IS
    'Durable grounded Qwen answers. Citations are validated against retrieved pages before storage.';
