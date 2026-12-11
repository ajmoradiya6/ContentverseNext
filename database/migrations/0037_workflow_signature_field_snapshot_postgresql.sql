ALTER TABLE workflow_task_signature_evidence
    ADD COLUMN field_snapshot jsonb NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(field_snapshot) = 'array');

COMMENT ON COLUMN workflow_task_signature_evidence.field_snapshot IS
    'Immutable PDF signature/initial field identities, pages, types, and completion state captured for the governed artifact hash.';
