INSERT INTO permissions (
    permission_code, display_name, description, required_feature_code)
VALUES (
    'folder.create',
    'Create folders',
    'Create child folders within an allowed room or folder.',
    'repository.documents')
ON CONFLICT (permission_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    required_feature_code = EXCLUDED.required_feature_code,
    is_active = true,
    updated_at = now();

UPDATE permissions
SET description = 'Create documents within an allowed room or folder.',
    updated_at = now()
WHERE permission_code = 'document.create';

INSERT INTO repository_role_permissions (repository_role_id, permission_code)
VALUES
    ('10000000-0000-0000-0000-000000000001', 'folder.create'),
    ('10000000-0000-0000-0000-000000000002', 'folder.create'),
    ('10000000-0000-0000-0000-000000000005', 'folder.create'),
    ('10000000-0000-0000-0000-000000000001', 'workflow.task.participate'),
    ('10000000-0000-0000-0000-000000000002', 'workflow.task.participate'),
    ('10000000-0000-0000-0000-000000000003', 'workflow.task.participate')
ON CONFLICT (repository_role_id, permission_code) DO NOTHING;

ALTER TABLE repository_security_scopes
    ADD COLUMN access_mode text NOT NULL DEFAULT 'Restricted';

ALTER TABLE repository_security_scopes
    ADD CONSTRAINT ck_repository_security_scopes_access_mode
    CHECK (access_mode = 'Restricted');

COMMENT ON COLUMN repository_security_scopes.access_mode IS
    'A persisted scope is always Restricted. Inherit is represented by the absence of a folder scope.';

CREATE TABLE legacy_document_access_grants_archive (
    grant_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    document_id uuid NOT NULL,
    subject_type text NOT NULL,
    subject_key text NOT NULL,
    effect text NOT NULL,
    original_created_by text NOT NULL,
    original_created_at timestamptz NOT NULL,
    disposition text NOT NULL DEFAULT 'PendingReview'
        CHECK (disposition IN ('PendingReview', 'CoveredByLocation', 'Retired')),
    reviewed_by text NULL,
    reviewed_at timestamptz NULL,
    review_note text NULL,
    archived_at timestamptz NOT NULL DEFAULT now(),
    CHECK (
        (disposition = 'PendingReview' AND reviewed_by IS NULL AND reviewed_at IS NULL)
        OR (disposition <> 'PendingReview' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL)
    )
);

INSERT INTO legacy_document_access_grants_archive (
    grant_id, tenant_id, document_id, subject_type, subject_key, effect,
    original_created_by, original_created_at)
SELECT
    grant_id, tenant_id, document_id, subject_type, subject_key, effect,
    created_by, created_at
FROM document_access_grants
ON CONFLICT (grant_id) DO NOTHING;

CREATE OR REPLACE FUNCTION reject_legacy_document_access_grant_write()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION
        'Document-level access grants are retired. Configure access on the containing room or folder.'
        USING ERRCODE = '0A000';
END;
$$;

CREATE TRIGGER trg_reject_legacy_document_access_grant_write
BEFORE INSERT OR UPDATE ON document_access_grants
FOR EACH ROW EXECUTE FUNCTION reject_legacy_document_access_grant_write();

COMMENT ON TABLE document_access_grants IS
    'Read-only compatibility data during the room/folder authorization cutover. New document-level grants are prohibited.';
COMMENT ON TABLE legacy_document_access_grants_archive IS
    'Immutable migration snapshot used to review legacy document ACLs before final runtime retirement.';
COMMENT ON FUNCTION reject_legacy_document_access_grant_write() IS
    'Prevents document-level ACLs from being reintroduced while legacy rows remain readable during cutover.';

CREATE OR REPLACE VIEW repository_permission_migration_report AS
SELECT
    tenant.tenant_id,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id) AS restricted_scope_count,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id
        AND scope.folder_id IS NOT NULL) AS restricted_folder_count,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id
        AND NOT EXISTS (
            SELECT 1
            FROM repository_access_assignments assignment
            WHERE assignment.security_scope_id = scope.security_scope_id)) AS empty_restricted_scope_count,
    (SELECT count(*)
       FROM document_access_grants legacy
      WHERE legacy.tenant_id = tenant.tenant_id) AS active_legacy_document_grant_count,
    (SELECT count(*)
       FROM legacy_document_access_grants_archive archive
      WHERE archive.tenant_id = tenant.tenant_id
        AND archive.disposition = 'PendingReview') AS pending_legacy_document_grant_review_count
FROM tenants tenant;

COMMENT ON VIEW repository_permission_migration_report IS
    'Per-tenant cutover safeguards. Empty scopes and pending legacy document grants must be reviewed before final enforcement.';
