INSERT INTO permissions (permission_code, display_name, description, required_feature_code)
VALUES
    ('repository.browse', 'Browse repository', 'See rooms, folders, and document names.', 'repository.documents'),
    ('document.read', 'Read documents', 'Open document content and metadata.', 'repository.documents'),
    ('document.create', 'Create documents', 'Create folders and upload documents.', 'repository.documents'),
    ('document.modify', 'Modify documents', 'Modify document content, metadata, names, and organization.', 'repository.documents'),
    ('document.checkout', 'Check in and check out', 'Check documents out and create checked-in versions.', 'repository.documents'),
    ('document.annotate', 'Annotate documents', 'Create and modify document annotations.', 'viewer.annotations'),
    ('document.delete', 'Delete documents', 'Archive, restore, and delete repository content.', 'repository.documents'),
    ('document.download', 'Download and export', 'Download originals and export approved renditions.', 'viewer.export'),
    ('document.print', 'Print documents', 'Print documents through an approved viewer workflow.', 'viewer.print'),
    ('document.share', 'Share documents', 'Share repository content with approved recipients.', 'repository.documents'),
    ('repository.access.manage', 'Manage repository access', 'Manage room and folder access assignments.', NULL)
ON CONFLICT (permission_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    required_feature_code = EXCLUDED.required_feature_code,
    is_active = true,
    updated_at = now();

CREATE TABLE repository_roles (
    repository_role_id uuid PRIMARY KEY,
    tenant_id text NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    role_code text NOT NULL CHECK (role_code ~ '^[a-z0-9][a-z0-9._-]{1,99}$'),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 120),
    description text NULL,
    is_system boolean NOT NULL DEFAULT false,
    is_active boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((tenant_id IS NULL) = is_system)
);

CREATE UNIQUE INDEX uq_repository_roles_system_code
    ON repository_roles(role_code) WHERE tenant_id IS NULL;
CREATE UNIQUE INDEX uq_repository_roles_tenant_code
    ON repository_roles(tenant_id, role_code) WHERE tenant_id IS NOT NULL;

CREATE TABLE repository_role_permissions (
    repository_role_id uuid NOT NULL REFERENCES repository_roles(repository_role_id) ON DELETE CASCADE,
    permission_code text NOT NULL REFERENCES permissions(permission_code),
    PRIMARY KEY (repository_role_id, permission_code)
);

INSERT INTO repository_roles (
    repository_role_id, tenant_id, role_code, display_name, description,
    is_system, is_active, created_by, updated_by)
VALUES
    ('10000000-0000-0000-0000-000000000001', NULL, 'manager', 'Manager',
     'Manage content and access within the assigned repository location.', true, true, 'system', 'system'),
    ('10000000-0000-0000-0000-000000000002', NULL, 'contributor', 'Contributor',
     'Create, modify, organize, annotate, download, and print content.', true, true, 'system', 'system'),
    ('10000000-0000-0000-0000-000000000003', NULL, 'reviewer', 'Reviewer',
     'Read and annotate content and participate in review work.', true, true, 'system', 'system'),
    ('10000000-0000-0000-0000-000000000004', NULL, 'viewer', 'Viewer',
     'Browse and read content.', true, true, 'system', 'system'),
    ('10000000-0000-0000-0000-000000000005', NULL, 'uploader', 'Uploader',
     'Browse a location and add new folders or documents.', true, true, 'system', 'system')
ON CONFLICT (repository_role_id) DO NOTHING;

INSERT INTO repository_role_permissions (repository_role_id, permission_code)
VALUES
    ('10000000-0000-0000-0000-000000000001', 'repository.browse'),
    ('10000000-0000-0000-0000-000000000001', 'document.read'),
    ('10000000-0000-0000-0000-000000000001', 'document.create'),
    ('10000000-0000-0000-0000-000000000001', 'document.modify'),
    ('10000000-0000-0000-0000-000000000001', 'document.checkout'),
    ('10000000-0000-0000-0000-000000000001', 'document.annotate'),
    ('10000000-0000-0000-0000-000000000001', 'document.delete'),
    ('10000000-0000-0000-0000-000000000001', 'document.download'),
    ('10000000-0000-0000-0000-000000000001', 'document.print'),
    ('10000000-0000-0000-0000-000000000001', 'document.share'),
    ('10000000-0000-0000-0000-000000000001', 'repository.access.manage'),
    ('10000000-0000-0000-0000-000000000002', 'repository.browse'),
    ('10000000-0000-0000-0000-000000000002', 'document.read'),
    ('10000000-0000-0000-0000-000000000002', 'document.create'),
    ('10000000-0000-0000-0000-000000000002', 'document.modify'),
    ('10000000-0000-0000-0000-000000000002', 'document.checkout'),
    ('10000000-0000-0000-0000-000000000002', 'document.annotate'),
    ('10000000-0000-0000-0000-000000000002', 'document.download'),
    ('10000000-0000-0000-0000-000000000002', 'document.print'),
    ('10000000-0000-0000-0000-000000000003', 'repository.browse'),
    ('10000000-0000-0000-0000-000000000003', 'document.read'),
    ('10000000-0000-0000-0000-000000000003', 'document.annotate'),
    ('10000000-0000-0000-0000-000000000004', 'repository.browse'),
    ('10000000-0000-0000-0000-000000000004', 'document.read'),
    ('10000000-0000-0000-0000-000000000005', 'repository.browse'),
    ('10000000-0000-0000-0000-000000000005', 'document.create')
ON CONFLICT DO NOTHING;

CREATE TABLE repository_groups (
    group_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    group_code text NOT NULL CHECK (group_code ~ '^[a-z0-9][a-z0-9._-]{1,99}$'),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 160),
    description text NULL,
    source text NOT NULL CHECK (source IN ('System', 'Native', 'External')),
    provider_id text NULL,
    external_group_id text NULL,
    is_active boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, group_code),
    UNIQUE (tenant_id, group_id),
    CHECK (
        (source = 'External' AND provider_id IS NOT NULL AND external_group_id IS NOT NULL)
        OR (source <> 'External' AND provider_id IS NULL AND external_group_id IS NULL)
    )
);

CREATE UNIQUE INDEX uq_repository_groups_external
    ON repository_groups(tenant_id, provider_id, external_group_id)
    WHERE source = 'External';

CREATE TABLE repository_group_memberships (
    tenant_id text NOT NULL,
    group_id uuid NOT NULL,
    user_id uuid NOT NULL,
    added_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (group_id, user_id),
    FOREIGN KEY (tenant_id, group_id) REFERENCES repository_groups(tenant_id, group_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE
);

CREATE INDEX ix_repository_group_memberships_user
    ON repository_group_memberships(tenant_id, user_id, group_id);

CREATE TABLE repository_security_scopes (
    security_scope_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    row_version bigint NOT NULL DEFAULT 1,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX uq_repository_security_scopes_room
    ON repository_security_scopes(tenant_id, room_id) WHERE folder_id IS NULL;
CREATE UNIQUE INDEX uq_repository_security_scopes_folder
    ON repository_security_scopes(tenant_id, room_id, folder_id) WHERE folder_id IS NOT NULL;

CREATE TABLE repository_access_assignments (
    assignment_id uuid PRIMARY KEY,
    security_scope_id uuid NOT NULL REFERENCES repository_security_scopes(security_scope_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    subject_type text NOT NULL CHECK (subject_type IN ('User', 'Group')),
    user_id uuid NULL,
    group_id uuid NULL,
    repository_role_id uuid NULL REFERENCES repository_roles(repository_role_id),
    effect text NOT NULL CHECK (effect IN ('Allow', 'NoAccess')),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, group_id) REFERENCES repository_groups(tenant_id, group_id) ON DELETE CASCADE,
    CHECK (
        (subject_type = 'User' AND user_id IS NOT NULL AND group_id IS NULL)
        OR (subject_type = 'Group' AND group_id IS NOT NULL AND user_id IS NULL)
    ),
    CHECK (
        (effect = 'Allow' AND repository_role_id IS NOT NULL)
        OR (effect = 'NoAccess' AND repository_role_id IS NULL)
    )
);

CREATE INDEX ix_repository_access_assignments_scope
    ON repository_access_assignments(tenant_id, security_scope_id, subject_type);

CREATE UNIQUE INDEX ux_repository_access_assignments_user
    ON repository_access_assignments(security_scope_id, user_id)
    WHERE subject_type = 'User';

CREATE UNIQUE INDEX ux_repository_access_assignments_group
    ON repository_access_assignments(security_scope_id, group_id)
    WHERE subject_type = 'Group';

COMMENT ON TABLE repository_roles IS
    'Reusable built-in and tenant-defined repository permission bundles. They do not grant a seat or product entitlement.';
COMMENT ON TABLE repository_security_scopes IS
    'Unique room or folder access boundaries. Folders without a scope inherit the nearest ancestor or room scope.';
COMMENT ON TABLE repository_access_assignments IS
    'Group-first repository role assignments with optional direct-user exceptions.';
