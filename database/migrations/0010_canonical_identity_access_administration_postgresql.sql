ALTER TABLE access_profiles
    ADD COLUMN version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    ADD COLUMN updated_by text NOT NULL DEFAULT 'migration';

ALTER TABLE external_group_access_profile_mappings
    ADD COLUMN version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    ADD COLUMN updated_by text NOT NULL DEFAULT 'migration';

CREATE INDEX ix_external_group_profile_mapping_resolution
    ON external_group_access_profile_mappings(tenant_id, provider_id, external_group_id, priority DESC)
    WHERE is_active;

CREATE TABLE access_profile_history (
    history_id uuid PRIMARY KEY,
    access_profile_id uuid NOT NULL,
    tenant_id text NOT NULL,
    profile_code text NOT NULL,
    display_name text NOT NULL,
    description text NULL,
    seat_pool_id uuid NULL,
    priority integer NOT NULL,
    is_system boolean NOT NULL,
    is_active boolean NOT NULL,
    permissions_json jsonb NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_access_profile_history_lookup
    ON access_profile_history(tenant_id, access_profile_id, changed_at DESC);

CREATE TABLE external_group_access_profile_mapping_history (
    history_id uuid PRIMARY KEY,
    mapping_id uuid NOT NULL,
    tenant_id text NOT NULL,
    provider_id text NOT NULL,
    external_group_id text NOT NULL,
    external_group_path text NULL,
    access_profile_id uuid NOT NULL,
    priority integer NOT NULL,
    is_active boolean NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_external_group_mapping_history_lookup
    ON external_group_access_profile_mapping_history(tenant_id, mapping_id, changed_at DESC);

INSERT INTO features (feature_code, display_name, description)
VALUES
    ('repository.documents', 'Document repository', 'Store, find, open, and version documents.'),
    ('viewer.annotations', 'Annotations', 'Create and manage document annotations.'),
    ('viewer.redaction', 'Redaction', 'Create and apply document redactions.'),
    ('viewer.redaction.unlock', 'Unlockable redaction', 'Use protected unlockable-redaction workflows.'),
    ('viewer.split', 'Document split', 'Split document pages into new documents or versions.'),
    ('viewer.merge', 'Document merge', 'Merge supported documents or pages.'),
    ('viewer.print', 'Document print', 'Print documents through an approved viewer workflow.'),
    ('viewer.export', 'Document export', 'Export documents and approved renditions.'),
    ('viewer.compare', 'Document comparison', 'Compare supported document versions.'),
    ('viewer.digital-signature', 'Digital signature', 'Apply approved digital-signature workflows.')
ON CONFLICT (feature_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description;

INSERT INTO permissions (permission_code, display_name, description, required_feature_code)
VALUES
    ('platform.tenant-admin', 'Tenant administration', 'Manage tenant configuration, identity, access profiles, and licensing assignments.', NULL),
    ('licensing.manage', 'Licensing administration', 'Manage access profiles, group mappings, and seat assignments within purchased limits.', NULL),
    ('documents.view', 'View documents', 'List, search, and open documents.', 'repository.documents'),
    ('documents.manage', 'Manage documents', 'Create documents, versions, metadata, and document organization.', 'repository.documents'),
    ('documents.annotate', 'Annotate documents', 'Create and modify document annotations.', 'viewer.annotations'),
    ('documents.redact', 'Redact documents', 'Create and apply document redactions.', 'viewer.redaction'),
    ('documents.unlock-redaction', 'Unlock protected redactions', 'Use approved unlockable-redaction operations.', 'viewer.redaction.unlock'),
    ('documents.split', 'Split documents', 'Split document pages.', 'viewer.split'),
    ('documents.merge', 'Merge documents', 'Merge supported documents or pages.', 'viewer.merge'),
    ('documents.print', 'Print documents', 'Print documents through the product viewer.', 'viewer.print'),
    ('documents.export', 'Export documents', 'Export original documents and approved renditions.', 'viewer.export'),
    ('documents.compare', 'Compare documents', 'Compare supported document versions.', 'viewer.compare'),
    ('documents.sign', 'Sign documents', 'Apply an approved digital signature.', 'viewer.digital-signature')
ON CONFLICT (permission_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    required_feature_code = EXCLUDED.required_feature_code,
    is_active = true,
    updated_at = now();
