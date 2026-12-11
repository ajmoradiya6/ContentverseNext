ALTER TABLE capture_manifest_batches
    ALTER COLUMN document_type_id DROP NOT NULL;

COMMENT ON COLUMN capture_manifest_batches.document_type_id IS
    'The common Document Type for a single-type manifest, or null when manifest items use mixed Document Types.';
