ALTER TABLE capture_document_candidates
    ADD COLUMN document_type_id uuid NULL,
    ADD COLUMN document_type_row_version bigint NULL,
    ADD COLUMN classification_confidence numeric(5,4) NULL
        CHECK (classification_confidence BETWEEN 0.0000 AND 1.0000),
    ADD COLUMN classification_result_json jsonb NULL;

ALTER TABLE capture_document_candidates
    ADD CONSTRAINT fk_capture_candidate_document_type
        FOREIGN KEY (tenant_id, document_type_id)
        REFERENCES document_types(tenant_id, document_type_id),
    ADD CONSTRAINT ck_capture_candidate_document_type_snapshot
        CHECK ((document_type_id IS NULL AND document_type_row_version IS NULL)
            OR (document_type_id IS NOT NULL AND document_type_row_version IS NOT NULL));

COMMENT ON COLUMN capture_document_candidates.document_type_id IS
    'Per-document classification selected from the immutable room-eligible snapshot for this capture session.';
COMMENT ON COLUMN capture_document_candidates.classification_result_json IS
    'Auditable classifier evidence, alternatives, confidence, and selection source.';
