CREATE INDEX IF NOT EXISTS ix_document_metadata_repository_sort
    ON document_metadata_values (tenant_id, room_id, field_id, document_id)
    INCLUDE (field_type, value_json)
    WHERE is_sensitive = false;
