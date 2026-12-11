CREATE TABLE document_pdf_sources (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    pdf_artifact_id uuid NOT NULL,
    source_artifact_id uuid NOT NULL,
    PRIMARY KEY (tenant_id, pdf_artifact_id),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, pdf_artifact_id) REFERENCES document_artifacts(tenant_id, artifact_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, source_artifact_id) REFERENCES document_artifacts(tenant_id, artifact_id),
    CHECK (pdf_artifact_id <> source_artifact_id)
);
CREATE INDEX ix_document_pdf_sources_source ON document_pdf_sources(tenant_id, source_artifact_id);
